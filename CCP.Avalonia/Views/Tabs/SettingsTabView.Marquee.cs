// PORTED from ConditioningControlPanel/MainWindow/MainWindow.Marquee.cs StartMarqueeAnimation (:1139-1230) and
// ResolveDefaultMarqueeMessage; IMPORTED-AND-ADAPTED from trunk d30fcf576. Same as WPF: the saved message (blank -> the
// mod's banner -> the neutral default), upper-cased, doubled with 10 spaces into one segment, repeated to fill the
// canvas, scrolled 0 -> -segment at 80 px/s and looped; under the ambient gate one segment parks at X = 0. Differs: X
// is written from elapsed time on a BeatLoop (the window's shared 30 fps beat, parked while hidden), not a Storyboard.
// The Barnum interludes (WPF MainWindow.MarqueeReads.cs) ride on this strip: SettingsTabView.MarqueeReads.cs.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    public partial class SettingsTabView
    {
        private MarqueeScroller? _marquee;

        /// <summary>The scrolling strip behind MarqueeText (tests read its state).</summary>
        internal MarqueeScroller Marquee => _marquee ??= new MarqueeScroller(MarqueeCanvas, MarqueeText);

        /// <summary>WPF MainWindow.StartMarqueeAnimation: rebuild the strip from the saved message.</summary>
        public void StartMarqueeAnimation() => Marquee.Start();

        private void InitializeMarqueeStrip()
        {
            var strip = Marquee;
            var reads = strip.Reads = new MarqueeInterlude(strip, MarqueeCanvas, MarqueeRead);
            TopLevel? top = null;
            bool hooked = false;
            void StartIfLive()
            {
                if (!MarqueeText.IsAttachedToVisualTree() || TopLevel.GetTopLevel(MarqueeText) is not { PlatformImpl: not null }) return;
                strip.Start();
            }
            EventHandler onLanguage = (_, _) => StartIfLive();
            Action onGate = StartIfLive;
            Action onGameOpen = () => { if (Dispatcher.UIThread.CheckAccess()) StartIfLive(); else Dispatcher.UIThread.Post(StartIfLive); };
            void Teardown(object? _, EventArgs __)
            {
                if (!hooked && top == null) return;
                hooked = false;
                if (top != null) { top.Closed -= Teardown; top = null; }
                LocalizationManager.Instance.LanguageChanged -= onLanguage;
                AmbientFxCanvas.Env.MotionGateChanged -= onGate;
                GameWindow.OpenStateChanged -= onGameOpen;
                reads.Disarm();
                reads.Cancel();
                strip.Stop();
            }
            MarqueeText.AttachedToVisualTree += (_, _) =>
            {
                Teardown(null, EventArgs.Empty);
                top = TopLevel.GetTopLevel(MarqueeText);
                if (top is not { PlatformImpl: not null }) { top = null; return; }
                hooked = true;
                top.Closed += Teardown;
                LocalizationManager.Instance.LanguageChanged += onLanguage;
                AmbientFxCanvas.Env.MotionGateChanged += onGate;
                GameWindow.OpenStateChanged += onGameOpen;
                strip.Start();
            };
            MarqueeText.DetachedFromVisualTree += Teardown;
            MarqueeCanvas.SizeChanged += (_, e) => { if (e.WidthChanged) StartIfLive(); };
            MarqueeFadeHost.SizeChanged += (_, e) => { if (e.WidthChanged) ApplyMarqueeFade(e.NewSize.Width); };
        }

        /// <summary>WPF SettingsTabView.xaml.cs MarqueeFadePx: the edge fade's width at each end.</summary>
        internal const double MarqueeFadePx = 40;

        /// <summary>
        /// WPF MarqueeFadeHost_SizeChanged: an alpha mask on the wrapper (whose bounds are the 48 px viewport,
        /// not the overflowing string), transparent at both ends and opaque between, absolute stops so the
        /// fade is a real min(40, width / 4) px whatever the width. Under 16 px wide, no mask.
        /// </summary>
        internal void ApplyMarqueeFade(double w)
        {
            try
            {
                if (double.IsNaN(w) || w <= 16) { MarqueeFadeHost.OpacityMask = null; return; }
                double stop = Math.Min(MarqueeFadePx, w / 4.0) / w;
                MarqueeFadeHost.OpacityMask = new ImmutableLinearGradientBrush(new[]
                {
                    new ImmutableGradientStop(0.0, Colors.Transparent),
                    new ImmutableGradientStop(stop, Colors.Black),
                    new ImmutableGradientStop(1.0 - stop, Colors.Black),
                    new ImmutableGradientStop(1.0, Colors.Transparent),
                }, startPoint: new RelativePoint(0, 0, RelativeUnit.Absolute), endPoint: new RelativePoint(w, 0, RelativeUnit.Absolute));
            }
            catch (Exception ex) { Serilog.Log.Debug("MarqueeFadeHost_SizeChanged: {E}", ex.Message); }
        }
    }

    /// <summary>WPF StartMarqueeAnimation over a Canvas + TextBlock pair, on a <see cref="BeatLoop"/>.</summary>
    internal sealed class MarqueeScroller
    {
        /// <summary>WPF: "Speed: 80 pixels per second".</summary>
        internal const double PixelsPerSecond = 80;

        /// <summary>Owner decision (lane perf, 2026-11-06): on the CPU path (the lighter-effects tier) the
        /// strip steps at 20 fps; every frame there costs a whole-window present. Wave 3 had lowered it to
        /// 15 fps for beat alignment, which the owner never chose (lane h8 put his 20 back).</summary>
        internal static readonly TimeSpan CpuPathInterval = TimeSpan.FromSeconds(1.0 / 20);
        internal static readonly TimeSpan BeatInterval = TimeSpan.FromSeconds(1.0 / 30);

        /// <summary>WPF: 10 spaces between repetitions.</summary>
        internal const string Separator = "          ";

        private readonly Canvas _canvas;
        private readonly TextBlock _text;
        private readonly BeatLoop _loop;
        private double _phase, _t;   // seconds of scroll banked by a Pause, and the beat's last t
        private bool _paused;

        /// <summary>The interludes this strip arms (WPF ArmMarqueeReadClock / CancelMarqueeInterlude).</summary>
        internal MarqueeInterlude? Reads { get; set; }

        public MarqueeScroller(Canvas canvas, TextBlock text)
        {
            _canvas = canvas;
            _text = text;
            _loop = new BeatLoop(text, t => { _t = t; if (SegmentWidth > 0) Transform.X = -((_phase + t) * PixelsPerSecond % SegmentWidth); });
        }

        /// <summary>Started and not parked by the ambient gate.</summary>
        internal bool IsScrolling => _loop.IsRunning;

        /// <summary>The beat's clock is subscribed: false while Home is hidden (P01).</summary>
        internal bool IsTicking => _loop.IsTicking;

        /// <summary>The beat the strip steps on (tests).</summary>
        internal TimeSpan Interval => _loop.Interval;

        /// <summary>The upper-cased message the strip was last built from.</summary>
        internal string CurrentMessage { get; private set; } = "";

        internal double SegmentWidth { get; private set; }

        internal TranslateTransform Transform => _text.RenderTransform as TranslateTransform
            ?? (TranslateTransform)(_text.RenderTransform = new TranslateTransform());

        /// <summary>WPF ResolveDefaultMarqueeMessage: the active mod's banner, else the neutral const.</summary>
        internal static string ResolveDefaultMarqueeMessage()
        {
            try
            {
                var banner = App.Mods?.GetMarqueeBannerMessage();
                if (!string.IsNullOrWhiteSpace(banner)) return banner!;
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Marquee: mod banner lookup failed; using the neutral default"); }
            return AppSettings.DefaultMarqueeMessage;
        }

        public void Stop() => _loop.Stop();

        /// <summary>WPF Storyboard.Pause: an interlude holds the strip where it is.</summary>
        internal void Pause()
        {
            if (!_loop.IsRunning) return;
            _paused = true;
            _phase += _t;
            _loop.Stop();
        }

        /// <summary>WPF Storyboard.Resume: carry on from the held frame, not from zero.</summary>
        internal void Resume()
        {
            if (!_paused) return;
            _paused = false;
            _loop.Start();
        }

        public void Start()
        {
            try
            {
                Reads?.Cancel();   // WPF: the rebuild takes the stage back from any act
                Stop();
                _phase = _t = 0;
                _paused = false;
                if (!_text.IsAttachedToVisualTree() || TopLevel.GetTopLevel(_text) is not { PlatformImpl: not null })
                {
                    Reads?.Disarm();
                    return;
                }
                if (GameWindow.IsAnyOpen()) Reads?.Disarm();
                var canvasWidth = _canvas.Bounds.Width;
                if (canvasWidth <= 0) return;

                var message = CoreSettings.Current.MarqueeMessage;
                if (string.IsNullOrWhiteSpace(message)) message = ResolveDefaultMarqueeMessage();
                CurrentMessage = message = message.ToUpperInvariant();
                var segment = message + Separator + message + Separator;

                var probe = new TextBlock { Text = segment, FontFamily = _text.FontFamily, FontSize = _text.FontSize, FontWeight = _text.FontWeight };
                probe.Measure(Size.Infinity);
                if (probe.DesiredSize.Width <= 0) return;
                SegmentWidth = probe.DesiredSize.Width;

                Transform.X = 0;
                if (GameWindow.IsAnyOpen())   // lane perf: paused while a game window is open; keep interlude clock disarmed
                {
                    _text.Text = segment;
                    Reads?.Cancel();
                    Reads?.Disarm();
                    return;
                }
                if (!AmbientFxCanvas.Env.AllowMarqueeScroll)   // lane perf: not parked by the CPU-render floor
                {
                    _text.Text = segment;   // parked: one segment at the origin
                    Reads?.Arm(0);
                    return;
                }
                _text.Text = string.Concat(Enumerable.Repeat(segment, (int)Math.Ceiling(canvasWidth / SegmentWidth) + 2));
                _loop.Interval = AmbientFxCanvas.Env.SoftwareFloorHoldsIdleLoops ? CpuPathInterval : BeatInterval;
                _loop.Start();
                Reads?.Arm(SegmentWidth / PixelsPerSecond);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Failed to start marquee animation"); }
        }
    }
}
