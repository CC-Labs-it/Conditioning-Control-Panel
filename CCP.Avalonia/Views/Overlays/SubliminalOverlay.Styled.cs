using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Looks;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Looks;
using ConditioningControlPanel.Services.Safety;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The worn word style on a subliminal card (WPF <c>SubliminalService.ShowCompositorSubliminal</c>,
    /// SubliminalService.cs:741-777). With the unified host on, WPF hands every card to Core's
    /// <see cref="SubliminalLayer"/> with <c>WornWordStyle.Current</c> and <c>WornWordStyle.Motion</c>; any
    /// style but Classic then draws letter by letter in the style's own face, colour, border, tilt,
    /// motion, ghosts and cursor (SubliminalLayer.cs:189-268, :359-426). This head hosts that same layer
    /// on the screen's shared stage at <see cref="CompositorLayers.Subliminal"/>. Classic keeps the
    /// outlined card of <see cref="SubliminalOverlayWindow.Build"/>, which draws what the layer draws for
    /// Classic. The two exceptions are WPF's (SubliminalService.cs:691-698): a focus request or a live
    /// video sends the card to the classic window, which never wears a style.
    /// </summary>
    internal static partial class SubliminalOverlay
    {
        /// <summary>The worn word style and how much it may move, read for every card so a style the
        /// player just put on shows on the next one (WornWordStyle drops its cache on WornLooks.Changed).
        /// Tests swap it.</summary>
        internal static Func<(WordStyle Style, WordMotion Motion)> Look = () => (WornWordStyle.Current, WornWordStyle.Motion);

        private static readonly List<StyledSubliminalCard> StyledCards = new();

        /// <summary>The styled cards on the stages now (tests, stills).</summary>
        internal static IReadOnlyList<StyledSubliminalCard> Styled => StyledCards;

        /// <summary>Does this card go through Core's layer: the unified host is on and the style is not
        /// Classic. WPF's compositor path is the unified host's (SubliminalService.cs:59, 692).</summary>
        internal static bool WearsStyle(bool unifiedHost, WordStyle style) => unifiedHost && style != WordStyle.Classic;

        /// <summary>One styled card on the stage of <paramref name="bounds"/> (WPF hands every screen to one
        /// layer call; here each screen's stage carries its own layer with that screen's placement). False
        /// when the platform refuses a stage: the caller shows a classic card, as WPF falls back.</summary>
        internal static bool ShowStyled(PixelRect bounds, double scaling, string text, double alpha, TimeSpan hold,
            TimeSpan fadeIn, TimeSpan fadeOut, WordStyle style, WordMotion motion)
        {
            SharedOverlayHost.Lease lease;
            if (Hosts.TryGetValue(bounds, out var entry))
            {
                lease = entry.Lease;
                Hosts[bounds] = (lease, entry.Cards + 1);
            }
            else
            {
                var acquired = SharedOverlayHost.Acquire(bounds, syncTint: false);
                if (acquired == null) return false;
                lease = acquired;
                Hosts.Add(bounds, (lease, 1));
            }

            var s = CoreSettings.Current;
            var stageScale = TopLevel.GetTopLevel(lease.Canvas) is Window stage && stage.IsVisible && stage.DesktopScaling > 0
                ? stage.DesktopScaling : (scaling > 0 ? scaling : 1);
            var k = stageScale;
            var card = new StyledSubliminalCard(bounds, k) { ZIndex = CompositorLayers.Subliminal, Style = style, Motion = motion };
            try
            {
                // WPF SubliminalService.cs:672-677: colours from the settings, no card behind the words under Gentle visuals.
                card.Layer.Flash(new[] { new SubliminalLayer.Placement(new SKRectI(bounds.X, bounds.Y, bounds.Right, bounds.Bottom), (float)k) },
                    text, Colour(s.SubBackgroundColor, SKColors.Black), Colour(s.SubTextColor, new SKColor(255, 0, 255)),
                    Colour(s.SubBorderColor, SKColors.White), s.SubBackgroundTransparent || GentleVisuals.On,
                    alpha, (int)hold.TotalMilliseconds, fadeIn.TotalMilliseconds, fadeOut.TotalMilliseconds,
                    SubliminalLayer.ResolveFace(s.SubliminalFont), style, motion);
            }
            catch (Exception ex)
            {
                Log.Debug("Subliminal: styled card failed, falling back: {E}", ex.Message);
                Hosts[bounds] = (lease, Math.Max(0, Hosts[bounds].Cards - 1));
                ReleaseEmptyHost(bounds);
                return false;
            }
            lease.Canvas.Children.Add(card);
            StyledCards.Add(card);
            RestackStages();

            var retired = false;
            var timers = new List<IDisposable>();
            Action retire = () =>
            {
                if (retired) return;
                retired = true;
                foreach (var t in timers) t.Dispose();
                timers.Clear();
                card.Stop();
                lease.Canvas.Children.Remove(card);
                StyledCards.Remove(card);
                if (Hosts.TryGetValue(bounds, out var cur))
                    Hosts[bounds] = (cur.Lease, Math.Max(0, cur.Cards - 1));
            };
            RetireHosted.Add(retire);
            void Finish()
            {
                if (retired) return;
                retire();
                RetireHosted.Remove(retire);
                ReleaseEmptyHost(bounds);
            }
            card.Finished = Finish;
            // As the outlined stage card: the envelope starts on the stage's first frame and one that never
            // comes retires the card; the whole envelope plus slack caps it whatever the frames do.
            timers.Add(StyledAfter(() => { if (!card.Started) Finish(); }, TimeSpan.FromSeconds(3)));
            timers.Add(StyledAfter(Finish, TimeSpan.FromSeconds(3) + fadeIn + hold + fadeOut));
            card.Start();
            return true;
        }

        /// <summary>The styled card's backstops (tests swap it for a manual clock).</summary>
        internal static Func<Action, TimeSpan, IDisposable> StyledAfter = (action, delay) => DispatcherTimer.RunOnce(action, delay);

        private static SKColor Colour(string? hex, SKColor fallback)
            => Color.TryParse(hex, out var c) ? new SKColor(c.R, c.G, c.B) : fallback;
    }

    /// <summary>
    /// One screen's styled card on its stage: Core's <see cref="SubliminalLayer"/>, stepped on the stage's
    /// own frames (<see cref="FrameClock"/>, every frame as WPF's CompositionTarget.Rendering, a hitch
    /// clamped at 100 ms as CompositorEngine.MaxDelta) and drawn in the monitor's device pixels as the
    /// WPF host draws it (WorldSpacePx). It repaints only when the layer says its picture changed.
    /// </summary>
    internal sealed class StyledSubliminalCard : Control
    {
        internal readonly SubliminalLayer Layer = new(() => { });
        private readonly PixelRect _px;
        private readonly double _scale;
        private volatile float _renderScale;
        private FrameClock? _clock;
        private long _last;
        private bool _stopped;

        /// <summary>The frame clock for a card (tests swap it for a stepped source).</summary>
        internal static Func<Control, FrameClock> ClockFor = c => new FrameClock(c) { Interval = TimeSpan.Zero };

        /// <param name="px">The monitor in virtual-desktop device pixels (the stage's space).</param>
        /// <param name="scale">Device pixels per DIP on that monitor.</param>
        /// <summary>--render-all (RenderProof): a card on a 1100 x 780 screen at scale 1, wearing Chalk at full motion, its
        /// first default phrase in the player's subliminal colours and font as ShowStyled flashes it, 1.2 s in (faded up and
        /// written on, holding). Never started: nothing ticks.</summary>
        internal StyledSubliminalCard() : this(new PixelRect(0, 0, 1100, 780), 1)
        {
            Style = WordStyle.Chalk;
            Motion = WordMotion.Full;
            var s = CoreSettings.Current;
            static SKColor Hex(string? hex, SKColor fallback) => Color.TryParse(hex, out var c) ? new SKColor(c.R, c.G, c.B) : fallback;
            var text = global::System.Linq.Enumerable.FirstOrDefault(ConditioningControlPanel.CoreMods.GetDefaultSubliminalPool().Keys) ?? "RELAX";
            Layer.Flash(new[] { new SubliminalLayer.Placement(new SKRectI(0, 0, 1100, 780), 1f) }, text,
                Hex(s.SubBackgroundColor, SKColors.Black), Hex(s.SubTextColor, new SKColor(255, 0, 255)),
                Hex(s.SubBorderColor, SKColors.White), s.SubBackgroundTransparent || GentleVisuals.On, 1.0, 2000, 300, 300,
                SubliminalLayer.ResolveFace(s.SubliminalFont), Style, Motion);
            Layer.Update(TimeSpan.FromSeconds(1.2));
            Layer.ClearDirty();
        }

        internal StyledSubliminalCard(PixelRect px, double scale)
        {
            _px = px;
            _scale = scale > 0 ? scale : 1;
            _renderScale = (float)_scale;
            IsHitTestVisible = false;
            Focusable = false;
        }

        /// <summary>The style and motion this card was handed (tests).</summary>
        internal WordStyle Style { get; init; }
        internal WordMotion Motion { get; init; }

        /// <summary>True once the first frame has stepped the layer.</summary>
        internal bool Started { get; private set; }

        /// <summary>Called once the layer has nothing left to draw.</summary>
        internal Action? Finished { get; set; }

        internal void Start()
        {
            if (_stopped || _clock != null) return;
            _clock = ClockFor(this);
            _clock.Tick += OnTick;
            _clock.Start();
        }

        internal void Stop()
        {
            if (_stopped) return;
            _stopped = true;
            if (_clock != null) { _clock.Tick -= OnTick; _clock.Stop(); _clock = null; }
            Layer.Clear();
        }

        private void OnTick(object? sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            double dt = _last == 0 ? 0 : Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1);
            _last = now;
            Step(dt);
        }

        /// <summary>One frame: age the card, repaint if its picture moved, finish when it is gone. UI thread;
        /// tests call it with a fixed step.</summary>
        internal void Step(double dt)
        {
            if (_stopped) return;
            Started = true;
            try
            {
                Layer.Update(TimeSpan.FromSeconds(Math.Max(0, dt)));
                if (Layer.Dirty) { Layer.ClearDirty(); InvalidateVisual(); }
            }
            catch (Exception ex) { Log.Debug("Subliminal: styled card step failed: {E}", ex.Message); Layer.Clear(); }
            if (!Layer.IsActive) Finished?.Invoke();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            // A panic sweep or a display change closed the stage under the card: nothing keeps ticking.
            Stop();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            RefreshRenderScale();
        }

        private void RefreshRenderScale()
        {
            var rs = TopLevel.GetTopLevel(this) is Window w && w.IsVisible && w.DesktopScaling > 0
                ? w.DesktopScaling
                : (TopLevel.GetTopLevel(this)?.RenderScaling is > 0 and var s ? s : _scale);
            _renderScale = (float)(rs > 0 ? rs : 1);
        }

        public override void Render(DrawingContext context)
        {
            RefreshRenderScale();
            context.Custom(new Op(this, new Rect(Bounds.Size)));
        }

        /// <summary>Render thread. The canvas arrives in the stage's DIPs; the layer draws in the monitor's
        /// virtual-desktop pixels, so scale back and move the monitor's origin to the stage's corner.</summary>
        internal void Draw(SKCanvas canvas)
        {
            canvas.Save();
            try
            {
                canvas.Scale(1f / _renderScale);
                canvas.Translate(-_px.X, -_px.Y);
                Layer.Render(canvas, new SKRectI(_px.X, _px.Y, _px.Right, _px.Bottom), _scale, TimeSpan.Zero);
            }
            finally { canvas.Restore(); }
        }

        private sealed class Op : ICustomDrawOperation
        {
            private readonly StyledSubliminalCard _owner;
            public Op(StyledSubliminalCard owner, Rect bounds) { _owner = owner; Bounds = bounds; }
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (lease == null) return;
                using var leased = lease.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(leased.GrContext);
                try { _owner.Draw(leased.SkCanvas); }
                catch (Exception ex) { Log.Debug("Subliminal: styled card draw failed: {E}", ex.Message); }
            }
        }
    }
}
