using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The Flicker Deck's flip puff, crack dust and break sparks as WPF draws them on its FlashLayer
    /// (FlashLayer.cs:1354-1375 DrawDeckPuff, :1409-1418 DrawDeckShards): light dots ADDED onto what is under them
    /// (<see cref="SKBlendMode.Plus"/>), so a puff over a bright picture still reads as light; the crack's dust is
    /// painted over (SrcOver), grit not light. Avalonia's own drawing context has no additive blend for shapes,
    /// so the dots are a Skia custom draw on the leased canvas of the window or stage they sit on: one small circle
    /// each, no layer, no shader. It fills its panel; the owner sets the dots each frame and invalidates.
    /// </summary>
    internal sealed class DeckSparkDots : Control
    {
        internal struct Dot
        {
            public float X, Y, R;
            public SKColor Color;
            public bool Additive;
        }

        private Dot[] _dots;
        internal int Count { get; private set; }
        internal ReadOnlySpan<Dot> Dots => _dots.AsSpan(0, Count);

        /// <summary>--render-all (RenderProof): a flip's puff a tenth of a second out, with the crack's dust falling from
        /// up and left of the centre, laid out as FlashOverlayWindow.DrawDeckSparks lays it (Core FlickerShatter.SwapSparks,
        /// motion Full, a fixed seed), about the middle of the render frame.</summary>
        internal DeckSparkDots() : this(32)
        {
            var sparks = global::ConditioningControlPanel.Services.Flash.FlickerShatter.SwapSparks(
                global::ConditioningControlPanel.Models.MotionLevel.Full, new Random(7), 8, -60, -40);
            global::ConditioningControlPanel.Services.Flash.FlickerShatter.StepSparks(sparks, 0.1);
            const double cx = 550, cy = 390;
            foreach (var sp in sparks)
            {
                var a = sp.Alpha;
                if (a <= 0) continue;
                if (sp.Mote) Add(cx + sp.X, cy + sp.Y, 0.8 + 0.7 * a, SampleColour(FlashOverlayWindow.SparkDust, a * 0.55), additive: false);
                else Add(cx + sp.X, cy + sp.Y, 1 + 2.2 * a, SampleColour(Colors.White, a), additive: true);
            }
        }

        private static SKColor SampleColour(Color c, double alpha) => new(c.R, c.G, c.B, (byte)Math.Clamp(alpha * 255, 0, 255));

        internal DeckSparkDots(int capacity)
        {
            _dots = new Dot[Math.Max(1, capacity)];
            IsHitTestVisible = false;
        }

        internal void Clear() => Count = 0;

        internal void Add(double x, double y, double r, SKColor color, bool additive)
        {
            if (Count == _dots.Length) Array.Resize(ref _dots, _dots.Length * 2);
            _dots[Count++] = new Dot { X = (float)x, Y = (float)y, R = (float)r, Color = color, Additive = additive };
        }

        public override void Render(DrawingContext context)
        {
            if (Count == 0) return;
            context.Custom(new Op(new Rect(Bounds.Size), _dots.AsSpan(0, Count).ToArray()));
        }

        [ThreadStatic] private static SKPaint? t_paint;

        /// <summary>WPF DrawDeckPuff / DrawDeckShards' spark loop: each dot a filled circle, additive unless it is dust.</summary>
        internal static void Paint(SKCanvas canvas, ReadOnlySpan<Dot> dots)
        {
            var paint = t_paint ??= new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            paint.MaskFilter = null;
            foreach (var d in dots)
            {
                if (d.Color.Alpha == 0 || d.R <= 0) continue;
                paint.BlendMode = d.Additive ? SKBlendMode.Plus : SKBlendMode.SrcOver;
                paint.Color = d.Color;
                canvas.DrawCircle(d.X, d.Y, d.R, paint);
            }
            paint.BlendMode = SKBlendMode.SrcOver;
        }

        private sealed class Op : ICustomDrawOperation
        {
            private readonly Dot[] _dots;
            public Op(Rect bounds, Dot[] dots) { Bounds = bounds; _dots = dots; }
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (lease is null) return;
                using var leased = lease.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(leased.GrContext);
                Paint(leased.SkCanvas, _dots);
            }
        }
    }
}
