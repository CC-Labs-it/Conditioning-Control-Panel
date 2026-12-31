using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Super.Draw;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The bought Two-tone look on the Pink Filter's own FLAT tint (WPF Core PinkTintLayer.cs:33-40, 119-131, 139-163,
    /// with <c>WearsLooks = true</c> only on the filter's layer, OverlayService.cs:252). It sits inside the tint's flat
    /// border and reads that border's brush: colour one is the filter's own colour, the strength is the painted one (the
    /// Accessibility limit already applied). While <see cref="WornFog"/> says two-tone shows (worn, or still fading out)
    /// and Steam is not carrying it, the border's flat fill steps aside and this paints Core <see cref="FogMixDraw"/>
    /// instead: the second colour moving through the tint at the tint's own strength. It repaints 30 times a second
    /// while two-tone moves (a still frame with motion Off, half speed at Reduced and under Gentle visuals through the
    /// motion level), every frame of a cross-fade, and on a change of the worn look. Nothing worn = the flat tint exactly.
    /// </summary>
    internal sealed class PinkTintTwoTone : Control
    {
        private readonly Border _host;
        private readonly SolidColorBrush _fill;
        private readonly object _gate = new();
        private FogMixDraw? _draw;
        private BeatLoop? _beat;
        private long _stamp = -1;
        private bool _gone;
        private bool _hooked;

        /// <summary>What the last frame painted (tests): two-tone on, and its colours and strength.</summary>
        internal bool Showing { get; private set; }
        internal WornFog.FogShown Worn { get; private set; }
        internal double MixT { get; private set; }

        /// <summary>The level the mix moves at (tests swap it): WPF reads MotionFx.Level through SuperStepAside.</summary>
        internal static Func<MotionLevel> Level = () => global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level;

        /// <summary>Steam is on and wears the Two-tone itself (WPF PinkTintLayer.SteamCarriesMix): the tint stays flat.</summary>
        internal static Func<bool> SteamCarriesMix = () =>
        {
            try { return global::ConditioningControlPanel.Services.Super.SuperStageHost.Stage.SteamOn; } catch { return false; }
        };

        /// <summary>--render-all (RenderProof): the Pink Filter's flat tint at its defaults (hot pink, 10 %) over the render
        /// frame. In the app the tint's border hosts this layer; here the layer carries a border of its own as a visual child,
        /// so the flat fill (nothing worn) or the Two-tone mix (worn) shows where the filter would paint it.</summary>
        internal PinkTintTwoTone() : this(new Border { IsHitTestVisible = false },
            new SolidColorBrush(Color.FromArgb((byte)(0.10 * 255), 0xFF, 0x69, 0xB4)))
        {
            VisualChildren.Add(_host);
            LogicalChildren.Add(_host);
        }

        internal PinkTintTwoTone(Border host, SolidColorBrush fill)
        {
            _host = host;
            _fill = fill;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            lock (_gate) { _gone = false; _draw ??= new FogMixDraw(); }
            if (!_hooked) { _hooked = true; WornLooks.Changed += OnWornChanged; }
            Sync();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (_hooked) { _hooked = false; WornLooks.Changed -= OnWornChanged; }
            _beat?.Stop(); _beat = null;
            lock (_gate)
            {
                _gone = true;
                _draw?.Dispose(); _draw = null;
            }
        }

        // WornLooks.Changed may fire on any thread (WornFog's own handler has already retargeted).
        private void OnWornChanged(string slot)
        {
            if (slot is not (WornLooks.Fog2 or WornLooks.Mix)) return;
            if (Dispatcher.UIThread.CheckAccess()) Sync();
            else Dispatcher.UIThread.Post(Sync);
        }

        /// <summary>The colour the tint is painted with right now: the filter's own, at the painted strength.</summary>
        private ((byte R, byte G, byte B) Own, double Alpha) Painted()
        {
            var c = _fill.Color;
            return ((c.R, c.G, c.B), c.A / 255.0);
        }

        /// <summary>The tint's colour or strength changed (UI thread): a two-tone frame paints it at once, a flat one needs nothing.</summary>
        internal void Repaint()
        {
            if (VisualRoot == null) return;
            Sync();
            if (Showing) InvalidateVisual();
        }

        /// <summary>UI thread: decide flat or two-tone, and run the 30 fps beat only while two-tone moves or fades.</summary>
        internal void Sync()
        {
            var (own, _) = Painted();
            var worn = WornFog.Shown(own);
            var two = worn.TwoTone && !SteamCarriesMix();
            _host.Background = two ? null : _fill;   // the flat fill steps aside: the mix carries the same strength
            var moving = two && (Level() != MotionLevel.Off || WornFog.Easing);
            var stamp = WornFog.Stamp;
            if (two && (stamp != _stamp || moving || !Showing)) InvalidateVisual();
            else if (!two && Showing) InvalidateVisual();
            _stamp = stamp;
            if (two || WornFog.Easing)
            {
                _beat ??= new BeatLoop(this, _ => Sync(), TimeSpan.FromSeconds(1.0 / 30), pauseWhenInactive: false);
                if (!_beat.IsRunning) _beat.Start();
            }
            else if (_beat != null) { _beat.Stop(); _beat = null; }
        }

        public override void Render(DrawingContext context)
        {
            var (own, alpha) = Painted();
            var worn = WornFog.Shown(own);
            var two = worn.TwoTone && !SteamCarriesMix();
            Showing = two;
            Worn = worn;
            if (!two || alpha <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            // WPF :156-157: the mix's shared clock, read once per painted frame (motion Off holds it still).
            MixT = WornFog.MixTime(WornFog.MixSpeed(Level()));
            context.Custom(new Op(this, new Rect(Bounds.Size), worn, alpha, MixT));
        }

        private void Draw(SKCanvas canvas, Rect bounds, WornFog.FogShown worn, double alpha, double t)
        {
            lock (_gate)
            {
                if (_gone || _draw is not { } draw) return;
                draw.Draw(canvas, new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height), worn.Main, worn.Second, alpha, t);
            }
        }

        private sealed class Op : ICustomDrawOperation
        {
            private readonly PinkTintTwoTone _owner;
            private readonly WornFog.FogShown _worn;
            private readonly double _alpha, _t;
            public Op(PinkTintTwoTone owner, Rect bounds, WornFog.FogShown worn, double alpha, double t)
                => (_owner, Bounds, _worn, _alpha, _t) = (owner, bounds, worn, alpha, t);
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (lease == null) return;
                using var leased = lease.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(leased.GrContext);
                try { _owner.Draw(leased.SkCanvas, Bounds, _worn, _alpha, _t); }
                catch (Exception ex) { Log.Debug("Pink tint two-tone: draw failed: {E}", ex.Message); }
            }
        }
    }
}
