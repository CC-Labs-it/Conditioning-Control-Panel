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
    /// hours (measured 2026-12-24). Only textures without an owner go; pictures stay on the card, so no page uploads twice.
    /// </summary>
    internal static class GpuSweep
    {
        internal const long EveryMs = 1000;
        /// <summary>New pieces since the last sweep that make another one worth it.</summary>
        internal const int Slack = 48;

        private static long _last;
        private static int _kept;

        /// <summary>Called from every custom drawing on the render thread. Null (software drawing, tests) does nothing.</summary>
        internal static void Tick(GRContext? gpu)
        {
            if (gpu == null) return;
            long now = Environment.TickCount64;
            if (now - _last < EveryMs) return;
            _last = now;
            try
            {
                gpu.GetResourceCacheUsage(out int held, out _);
                if (!Due(held, _kept)) { _kept = Math.Min(_kept, held); return; }
                gpu.PurgeUnlockedResources(true);
                gpu.GetResourceCacheUsage(out _kept, out _);
            }
            catch (Exception ex) { Serilog.Log.Debug("[GpuSweep] {E}", ex.Message); }
        }

        internal static bool Due(int held, int kept) => held - kept >= Slack;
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
