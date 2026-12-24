using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Clears Skia's used-up helper textures once a second. An animated line, wave or curve gives Skia a new shape every
    /// frame; it draws the shape on the CPU, uploads it as a small texture and keeps that texture for a reuse that never
    /// comes. Skia counts a few KB for each, so its own limit (RenderBudget.GpuResourceCacheBytes) is never reached, while
    /// the graphics driver spends several hundred KB on every one: 94 MB a second on Studio, Haptics, and 34 GB after two
    /// hours (measured 2026-12-24). Everything that no frame used for half a second goes. Clearing only the textures without an
    /// owner was not enough: a finished shape stays the owner of its texture until .NET collects it, and Home piled up some
    /// 800 of those (1.3 to 2 GB, against 1.2 GB with this). What is on screen is used by every frame, so it stays.
    /// </summary>
    internal static class GpuSweep
    {
        internal const long EveryMs = 1000;
        /// <summary>How long a piece may go unused before it is cleared.</summary>
        internal const long UnusedMs = 500;

        private static long _last;

        /// <summary>Called from every custom drawing on the render thread. Null (software drawing, tests) does nothing.</summary>
        internal static void Tick(GRContext? gpu)
        {
            if (gpu == null) return;
            long now = Environment.TickCount64;
            if (now - _last < EveryMs) return;
            _last = now;
            try
            {
                gpu.PurgeUnusedResources(UnusedMs);
            }
            catch (Exception ex) { Serilog.Log.Debug("[GpuSweep] {E}", ex.Message); }
        }
    }

    /// <summary>One transparent pixel in the main window that keeps <see cref="GpuSweep"/> going where nothing else draws by itself.</summary>
    internal sealed class GpuSweepPixel : Control
    {
        private readonly DispatcherTimer _beat = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };

        public GpuSweepPixel()
        {
            Width = Height = 1;
            IsHitTestVisible = false;
            _beat.Tick += (_, _) => { if (IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not Window { WindowState: WindowState.Minimized }) InvalidateVisual(); };
        }

        // A closed window does not detach its tree, and a running timer would keep that whole window in memory.
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _beat.Start();
            if (TopLevel.GetTopLevel(this) is Window window) window.Closed += (_, _) => _beat.Stop();
        }
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { _beat.Stop(); base.OnDetachedFromVisualTree(e); }
        internal bool IsBeating => _beat.IsEnabled;

        public override void Render(DrawingContext context) => context.Custom(new Op());

        private sealed class Op : ICustomDrawOperation
        {
            public Rect Bounds => new(0, 0, 1, 1);
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }
            public void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
                using var lease = feature.Lease();
                GpuSweep.Tick(lease.GrContext);
            }
        }
    }
}
